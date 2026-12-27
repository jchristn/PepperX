namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.IO;
    using System.Linq;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using OpenNFS.Server.Delegations;
    using OpenNFS.Server.State;
    using PepperX.Core.Analytics;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// Telemetry and analytics of the file protocols (archive/FILE_PROTOCOLS_PLAN.md FP14): the metric and span of each NFS and SMB
    /// operation, write amplification, conflicts, grace periods, recalls, the state gauges, bounded labels, and the analytics
    /// series both protocols record.
    /// </summary>
    public static class FsTelemetrySuite
    {
        private const string _SuiteId = "FsTelemetry";
        private const string _Loopback = "127.0.0.1";
        private const string _User = "telemetry";
        private const string _Password = "telemetry-pass-1";
        private const string _Duration = "pepperx.files.operation.duration";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "File protocol telemetry",
                cases: new List<TestCaseDescriptor>
                {
                    Case("NfsOperations", "NFS operations record a duration, a span with child spans, and analytics", NfsOperationsAsync),
                    Case("SmbOperations", "SMB operations, LOCK and TREE_CONNECT included, record a duration, a span, and analytics", SmbOperationsAsync),
                    Case("BoundedLabels", "No label or span attribute of the file metrics holds a path, a container, a client, or a user", BoundedLabelsAsync),
                    Case("WriteAmplification", "Extent bytes tell file writes, compaction, and object writes apart, and pieces are counted", WriteAmplificationAsync),
                    Case("WriteBackGauges", "The write-back gauges show the limit and the age of data that cannot be flushed", WriteBackGaugesAsync),
                    Case("StateMetrics", "Refused opens and locks, recalls, reclaims, and grace periods are counted", StateMetricsAsync),
                    Case("StateGauges", "The state gauges follow the store", StateGaugesAsync),
                    Case("SlowRequests", "A slow SMB request is captured like any protocol's", SlowRequestsAsync),
                    new TestCaseDescriptor(_SuiteId, "DashboardMetrics", "DashboardMetrics The Grafana dashboard and alerts for files name only metrics PepperX emits", _ => DashboardMetricsAsync(), null, DockerDirectory() != null ? null : "The docker folder is not beside the source here")
                });
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, caseId, caseId + " " + displayName, body);
        }

        private static string? DockerDirectory()
        {
            for (DirectoryInfo? at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent)
            {
                string docker = Path.Combine(at.FullName, "docker");
                if (Directory.Exists(Path.Combine(docker, "grafana", "provisioning"))) return docker;
            }

            return null;
        }

        private static async Task DashboardMetricsAsync()
        {
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
            using (MeterListener listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, _) =>
                {
                    if (!instrument.Name.StartsWith("pepperx.files.", StringComparison.Ordinal)) return;
                    string name = instrument.Name.Replace('.', '_');
                    known.Add(name);
                    if (instrument.GetType().Name.StartsWith("Histogram", StringComparison.Ordinal)) foreach (string suffix in new string[] { "_bucket", "_count", "_sum" }) known.Add(name + suffix);
                };
                RuntimeHelpers.RunClassConstructor(typeof(FileDataTelemetry).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(FileStateTelemetry).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(FileOperationTelemetry).TypeHandle);
                listener.Start();
            }

            string docker = DockerDirectory()!;
            foreach (string file in new string[] { Path.Combine("dashboards", "pepperx", "pepperx-files.json"), Path.Combine("provisioning", "alerting", "pepperx-files.yaml") })
            {
                MatchCollection used = Regex.Matches(await File.ReadAllTextAsync(Path.Combine(docker, "grafana", file)).ConfigureAwait(false), "pepperx_files_[a-z_]+");
                Check.True(used.Count > 0, file + " uses the file metrics");
                foreach (Match match in used) Check.True(known.Contains(match.Value), file + " names " + match.Value);
            }
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        private static Task<NfsNode> StartAsync(CancellationToken token, Action<PepperXSettings>? more = null)
        {
            return NfsNode.StartAsync(settings =>
            {
                NfsNodeSuite.EnableNfs(settings);
                settings.Smb.Enabled = true;
                settings.Smb.Hostname = _Loopback;
                settings.Smb.Port = NfsNodeSuite.FreePort();
                more?.Invoke(settings);
            }, token);
        }

        private static async Task<SmbTestClient> ConnectSmbAsync(NfsNode node, CancellationToken token)
        {
            PepperX.Server.PepperXServer server = node.Server.Server;
            await server.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _User, Uid = 1000, Gid = 1000, Password = _Password }, token).ConfigureAwait(false);
            await server.SmbShares!.CreateAsync(new SmbShareRequest
            {
                Name = node.Container,
                ContainerName = node.Container,
                ClientNetworks = new List<string> { _Loopback + "/32" },
                Accounts = new List<string> { _User }
            }, token).ConfigureAwait(false);
            await server.Smb!.RefreshAsync(token).ConfigureAwait(false);
            return await SmbTestClient.ConnectAsync(node.Server.Settings!.Smb.Port, node.Container, _User, _Password, token).ConfigureAwait(false);
        }

        private static double Count(TelemetryCapture capture, string protocol, string operation, string status)
        {
            return capture.Of(_Duration).Count(m => m.Matches("pepperx.protocol", protocol, "pepperx.operation", operation, "pepperx.status", status));
        }

        private static async Task NfsOperationsAsync(CancellationToken ct)
        {
            await using NfsNode node = await StartAsync(ct, settings => settings.Files.MaxLinkCount = 2).ConfigureAwait(false);
            await using NfsTestMount mount = await node.MountAsync(0, 0, ct).ConfigureAwait(false);
            using TelemetryCapture capture = new TelemetryCapture();
            NfsTestResult made = await mount.CreateFileAsync("a.txt", ct).ConfigureAwait(false);
            Check.True(made.Ok, "create");
            Check.True((await mount.WriteAsync("a.txt", 0, Bytes("abc"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false)).Ok, "write");
            Check.True((await mount.ReadAllAsync("a.txt", ct).ConfigureAwait(false)).Ok, "read");
            Check.True((await mount.LinkAsync("a.txt", "a2.txt", ct).ConfigureAwait(false)).Ok, "a second name");
            Check.False((await mount.LinkAsync("a.txt", "a3.txt", ct).ConfigureAwait(false)).Ok, "a third name passes Files.MaxLinkCount");
            await using (NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, node.LockPort, ct).ConfigureAwait(false))
            {
                Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(made.Handle!, "host-a", 1, 0, 10, true, false, ct).ConfigureAwait(false), "lock");
                Check.Equal(OpenNfsNlmV4Status.Denied, await locks.LockAsync(made.Handle!, "host-b", 2, 0, 10, true, false, ct).ConfigureAwait(false), "a held range");
                Check.Equal(OpenNfsNlmV4Status.Granted, await locks.UnlockAsync(made.Handle!, "host-a", 1, 0, 10, ct).ConfigureAwait(false), "unlock");
            }

            foreach (string operation in new string[] { "CREATE", "WRITE", "READ", "LOOKUP", "LOCK", "LOCKU" })
                Check.True(Count(capture, "nfs", operation, "ok") >= 1, "a duration for " + operation);
            Check.True(Count(capture, "nfs", "LINK", "client_error") >= 1, "a request PepperX refuses is a client error: "
                + String.Join(", ", capture.Of(_Duration).Select(m => m.Tags["pepperx.operation"] + " " + m.Tags["pepperx.status"]).Distinct()));
            Check.True(Count(capture, "nfs", "LOCK", "client_error") >= 1, "a refused lock is a client error");
            Check.Equal(0.0, capture.Of(_Duration).Count(m => m.Matches("pepperx.status", "server_error")), "no server errors");
            Check.True(capture.Sum("pepperx.files.conflicts", "pepperx.protocol", "nfs", "pepperx.kind", "lock") >= 1, "the refused lock counts as a conflict");
            Check.Equal("s", capture.Instrument(_Duration)!.Unit, "unit");

            Activity? write = await capture.WaitForSpanAsync("nfs WRITE", TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            Check.NotNull(write, "a WRITE span");
            Check.True(capture.Spans.Any(s => s.OperationName == "files.commit" && s.ParentSpanId == write!.SpanId), "the commit is a child of the WRITE");
            Activity create = capture.Spans.First(s => s.OperationName == "nfs CREATE");
            Check.True(capture.Spans.Any(s => s.OperationName == "namespace.create" && s.TraceId == create.TraceId), "the namespace transaction is in the CREATE's trace");
            Check.True(capture.Spans.Any(s => s.OperationName == "files.read"), "a content read span");

            AnalyticsRecorder recorder = node.Server.Server.Analytics!.Recorder;
            Check.False(recorder.GetSeries(AnalyticsProtocolEnum.Nfs, "LOCK").IsOverflow, "LOCK is a series");
            string live = await node.Server.Client.GetStringAsync("/v1.0/admin/analytics/live", ct).ConfigureAwait(false);
            Check.True(live.Contains("\"Nfs\"", StringComparison.Ordinal), "live connections list NFS");
            Check.True(node.Server.Server.Nfs!.ActiveConnectionCount >= 1, "an open NFS connection counts");
        }

        private static async Task SmbOperationsAsync(CancellationToken ct)
        {
            await using NfsNode node = await StartAsync(ct).ConfigureAwait(false);
            using TelemetryCapture capture = new TelemetryCapture();
            await using SmbTestClient client = await ConnectSmbAsync(node, ct).ConfigureAwait(false);
            await client.WriteAtAsync("b.txt", 0, Bytes("abc"), ct).ConfigureAwait(false);
            await client.Share.Files.ReadAllBytesAsync("b.txt", ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle open = await client.OpenAsync("b.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await client.Connection.LockAsync(open, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 10, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct).ConfigureAwait(false);
            await client.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);

            foreach (string operation in new string[] { "TREE_CONNECT", "CREATE", "WRITE", "READ", "LOCK", "CLOSE" })
            {
                Check.True(Count(capture, "smb", operation, "ok") >= 1, "a duration for " + operation);
                Check.False(node.Server.Server.Analytics!.Recorder.GetSeries(AnalyticsProtocolEnum.Smb, operation).IsOverflow, operation + " is a series");
            }
            Check.NotNull(await capture.WaitForSpanAsync("smb CREATE", TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "a CREATE span");
            await node.Server.Server.Analytics!.Flush.FlushNowAsync(ct).ConfigureAwait(false);
            string rows = await node.Server.Client.GetStringAsync("/v1.0/admin/analytics/breakdown?protocol=Smb&groupBy=container&range=hour", ct).ConfigureAwait(false);
            Check.True(rows.Contains(node.Container, StringComparison.Ordinal), "SMB traffic counts for the container: " + rows);
        }

        private static async Task BoundedLabelsAsync(CancellationToken ct)
        {
            await using NfsNode node = await StartAsync(ct).ConfigureAwait(false);
            using TelemetryCapture capture = new TelemetryCapture();
            const string secretName = "zz-private-name.txt";
            await using (NfsTestMount mount = await node.MountAsync(0, 0, ct).ConfigureAwait(false))
            {
                await mount.CreateFileAsync(secretName, ct).ConfigureAwait(false);
                await mount.WriteAsync(secretName, 0, Bytes("abc"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false);
                await mount.HandleAsync(secretName + ".missing", ct).ConfigureAwait(false);
                await mount.RemoveDirectoryAsync(secretName, ct).ConfigureAwait(false);
            }
            await using (SmbTestClient client = await ConnectSmbAsync(node, ct).ConfigureAwait(false))
            {
                await client.Share.Files.ReadAllBytesAsync(secretName, ct).ConfigureAwait(false);
                await Check.ThrowsAsync<Exception>(() => client.Share.Files.ReadAllBytesAsync(secretName + ".missing", ct), "a missing file").ConfigureAwait(false);
            }
            capture.Collect();

            string[] banned = new string[] { secretName, node.Container, _Loopback, _User, _Password };
            foreach (string name in new string[] { _Duration, "pepperx.files.extent_bytes", "pepperx.files.flushes", "pepperx.files.compactions", "pepperx.files.conflicts", "pepperx.files.opens", "pepperx.files.pieces" })
            {
                foreach (TelemetryMeasurement m in capture.Of(name))
                {
                    foreach (KeyValuePair<string, string> tag in m.Tags)
                        Check.False(banned.Any(b => tag.Value.Contains(b, StringComparison.OrdinalIgnoreCase)), name + " label " + tag.Key + "=" + tag.Value);
                }
            }
            int seen = 0;
            foreach (Activity span in capture.Spans)
            {
                bool file = span.OperationName.StartsWith("nfs ", StringComparison.Ordinal) || span.OperationName.StartsWith("smb ", StringComparison.Ordinal)
                    || span.OperationName.StartsWith("files.", StringComparison.Ordinal) || span.OperationName.StartsWith("namespace.", StringComparison.Ordinal);
                if (!file) continue;
                seen++;
                foreach (KeyValuePair<string, object?> tag in span.TagObjects)
                    Check.False(banned.Any(b => (tag.Value?.ToString() ?? String.Empty).Contains(b, StringComparison.OrdinalIgnoreCase)), "span " + span.OperationName + " " + tag.Key + "=" + tag.Value);
                Check.False(banned.Any(b => (span.StatusDescription ?? String.Empty).Contains(b, StringComparison.OrdinalIgnoreCase)), "span " + span.OperationName + " status");
            }
            Check.True(seen > 5, "file spans were checked: " + seen);
        }

        private static async Task WriteAmplificationAsync(CancellationToken ct)
        {
            await using NfsNode node = await StartAsync(ct, settings =>
            {
                settings.Files.InlineMaxBytes = 0;
                settings.Files.WriteBackMaxAgeMs = 600000;
            }).ConfigureAwait(false);
            PepperX.Server.PepperXServer server = node.Server.Server;
            await using NfsTestMount mount = await node.MountAsync(0, 0, ct).ConfigureAwait(false);
            Check.True((await mount.CreateFileAsync("w.bin", ct).ConfigureAwait(false)).Ok, "create");
            long objectId = (await server.FileSystem!.ResolveAsync(node.Container, "w.bin", false, ct).ConfigureAwait(false)).Object.ObjectId;
            using TelemetryCapture capture = new TelemetryCapture();
            byte[] block = new byte[4096];
            new Random(14).NextBytes(block);
            const int writes = 12;
            for (int i = 0; i < writes; i++)
                Check.True((await mount.WriteAsync("w.bin", i * (long)block.Length, block, OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false)).Ok, "write " + i);
            double written = writes * block.Length;
            Check.Equal(written, capture.Sum("pepperx.files.client_bytes"), "client bytes");
            Check.Equal(written, capture.Sum("pepperx.files.flushed_bytes"), "flushed bytes");
            Check.Equal(written, capture.Sum("pepperx.files.extent_bytes", "pepperx.source", "file"), "extent bytes of file writes");
            Check.Equal((double)writes, capture.Of("pepperx.files.pieces").Max(m => m.Value), "the last commit left one piece per write");

            FileCompactionResult result = await server.Compactor!.CompactAsync(objectId, ct).ConfigureAwait(false);
            Check.Equal(FileCompactionStatusEnum.Compacted, result.Status, "compacted");
            Check.Equal(written, capture.Sum("pepperx.files.extent_bytes", "pepperx.source", "compaction"), "extent bytes of the compactor");
            Check.Equal(written, capture.Sum("pepperx.files.compaction_bytes"), "compaction bytes");
            Check.True(capture.Sum("pepperx.files.compactions", "pepperx.status", "ok") >= 1, "compactions use the documented outcome names");
            Check.Equal(1.0, capture.Of("pepperx.files.pieces").Last().Value, "one piece after compaction");
            Check.NotNull(await capture.WaitForSpanAsync("files.compact", TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "a compaction span");
        }

        private static async Task WriteBackGaugesAsync(CancellationToken ct)
        {
            await using NfsNode node = await StartAsync(ct, settings => settings.Files.WriteBackMaxAgeMs = 600000).ConfigureAwait(false);
            using TelemetryCapture capture = new TelemetryCapture();
            await using NfsTestMount mount = await node.MountAsync(0, 0, ct).ConfigureAwait(false);
            Check.True((await mount.CreateFileAsync("d.bin", ct).ConfigureAwait(false)).Ok, "create");
            Check.True((await mount.WriteAsync("d.bin", 0, new byte[1000], OpenNfsWriteStability.Unstable, ct).ConfigureAwait(false)).Ok, "an unstable write");
            await Task.Delay(30, ct).ConfigureAwait(false);
            await node.Server.Server.FileData!.FlushAgedAsync(ct).ConfigureAwait(false);
            Check.Equal((double)node.Server.Settings!.Files.WriteBackMaxBytes, capture.Observe("pepperx.files.writeback_limit"), "the limit");
            Check.Equal(1000.0, capture.Observe("pepperx.files.writeback_bytes"), "dirty bytes");
            Check.True((capture.Observe("pepperx.files.writeback_age") ?? 0) >= 20, "the age of the dirty bytes");
            Check.True((await mount.CommitAsync("d.bin", ct).ConfigureAwait(false)).Ok, "commit");
            await node.Server.Server.FileData!.FlushAgedAsync(ct).ConfigureAwait(false);
            Check.Equal(0.0, capture.Observe("pepperx.files.writeback_bytes"), "nothing dirty");
            Check.Equal(0.0, capture.Observe("pepperx.files.writeback_age"), "no age");
        }

        private static async Task StateMetricsAsync(CancellationToken ct)
        {
            await using NfsNode node = await StartAsync(ct).ConfigureAwait(false);
            using TelemetryCapture capture = new TelemetryCapture();
            // The recorder over a store of its own, as OpenNFS drives it for NFSv4.
            await using MemoryNfsStateStore store = new MemoryNfsStateStore("n1");
            NfsStateRecorder recorder = new NfsStateRecorder(store, node.Server.Server.Nfs!.FileSystem);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            await store.RegisterInstanceAsync("n1", TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
            foreach (string client in new string[] { "c1", "c2" })
                await recorder.UpsertClientAsync(new NfsStateClient(client, "id-" + client, "v-" + client, "n1", now.AddMinutes(5)), ct).ConfigureAwait(false);
            const string file = "file-1";
            Check.True((await recorder.TryAddOpenAsync(new NfsStateOpen("o1", file, "c1", "owner1", "n1", 3, 2), NfsStateConflictScope.AllInstances, now, ct).ConfigureAwait(false)).Succeeded, "an open that denies writes");
            Check.False((await recorder.TryAddOpenAsync(new NfsStateOpen("o2", file, "c2", "owner2", "n1", 2, 0), NfsStateConflictScope.AllInstances, now, ct).ConfigureAwait(false)).Succeeded, "a write open is refused");
            Check.Equal(1.0, capture.Sum("pepperx.files.conflicts", "pepperx.protocol", "nfs", "pepperx.kind", "share"), "a share conflict");
            Check.Equal(1.0, Count(capture, "nfs", "OPEN", "ok"), "one OPEN");
            Check.Equal(1.0, Count(capture, "nfs", "OPEN", "client_error"), "one refused OPEN");
            Check.False((await recorder.CheckOpenAsync(new NfsStateOpen("o3", file, "c2", "owner2", "n1", 2, 0), NfsStateConflictScope.AllInstances, now, ct).ConfigureAwait(false)).Succeeded, "a check of a write open is refused");
            Check.True((await recorder.CheckOpenAsync(new NfsStateOpen("o3", file, "c2", "owner2", "n1", 1, 0), NfsStateConflictScope.AllInstances, now, ct).ConfigureAwait(false)).Succeeded, "one of a read open passes");
            Check.Equal(2.0, Count(capture, "nfs", "OPEN", "client_error"), "a refused check is a refused OPEN");
            Check.Equal(1.0, Count(capture, "nfs", "OPEN", "ok"), "one that passes is recorded when the open is added");
            Check.Equal(2.0, capture.Sum("pepperx.files.conflicts", "pepperx.protocol", "nfs", "pepperx.kind", "share"), "and a conflict");
            await recorder.RemoveOpenAsync("o1", ct).ConfigureAwait(false);
            Check.Equal(1.0, Count(capture, "nfs", "CLOSE", "ok"), "one CLOSE");

            const string cached = "file-2";
            NfsStateDelegation delegation = new NfsStateDelegation("d1", cached, "c1", "n1", NfsDelegationKind.Write);
            Check.False(await recorder.TryAddDelegationAsync(delegation, now, ct).ConfigureAwait(false), "a write delegation is refused");
            Check.True(await store.TryAddDelegationAsync(delegation, now, ct).ConfigureAwait(false), "a delegation in the store");
            await store.RequestDelegationRecallAsync(cached, "n2", NfsStateIoKind.Write, now, ct).ConfigureAwait(false);
            for (int i = 0; i < 3; i++) Check.Equal(1, (await recorder.GetRecallRequestsAsync("n1", ct).ConfigureAwait(false)).Count, "the recall is listed");
            Check.Equal(1.0, capture.Sum("pepperx.files.recalls", "pepperx.protocol", "nfs", "pepperx.kind", "delegation"), "a recall counts once, however often it is polled");

            await recorder.BeginGraceAsync(new NfsGraceRequest(NfsGraceReason.InstanceFailed, new string[] { "n1" }, now, TimeSpan.FromSeconds(30)), ct).ConfigureAwait(false);
            Check.Equal(1.0, capture.Sum("pepperx.files.grace_periods"), "a grace period");
            Check.False(await recorder.HasReclaimableOpenAsync("id-other", "owner1", file, 1, 0, ct).ConfigureAwait(false), "nothing to reclaim");
            Check.Equal(1.0, capture.Sum("pepperx.files.reclaims", "pepperx.status", "refused"), "a refused reclaim");
        }

        private static async Task StateGaugesAsync(CancellationToken ct)
        {
            await using NfsNode node = await StartAsync(ct).ConfigureAwait(false);
            using TelemetryCapture capture = new TelemetryCapture();
            PepperX.Server.PepperXServer server = node.Server.Server;
            Check.True(ReferenceEquals(server.FileState, server.TelemetryMonitor!.FileState), "the monitor reads this server's state");
            await using NfsTestMount mount = await node.MountAsync(0, 0, ct).ConfigureAwait(false);
            NfsTestResult made = await mount.CreateFileAsync("g.txt", ct).ConfigureAwait(false);
            await using (NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, node.LockPort, ct).ConfigureAwait(false))
            {
                Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(made.Handle!, "host-a", 1, 0, 10, true, false, ct).ConfigureAwait(false), "lock");
                await server.FileState!.PublishStatisticsAsync(ct).ConfigureAwait(false);
                Check.Equal(1.0, capture.Observe("pepperx.files.locks", "pepperx.protocol", "nfs"), "one lock");
                Check.Equal(0.0, capture.Observe("pepperx.files.locks", "pepperx.protocol", "smb"), "no SMB lock");
                Check.Equal(0.0, capture.Observe("pepperx.files.grace_active", "pepperx.protocol", "nfs"), "no grace period");
                Check.Equal(OpenNfsNlmV4Status.Granted, await locks.UnlockAsync(made.Handle!, "host-a", 1, 0, 10, ct).ConfigureAwait(false), "unlock");
            }
            await server.FileState!.PublishStatisticsAsync(ct).ConfigureAwait(false);
            Check.Equal(0.0, capture.Observe("pepperx.files.locks", "pepperx.protocol", "nfs"), "released");
        }

        private static async Task SlowRequestsAsync(CancellationToken ct)
        {
            await using NfsNode node = await StartAsync(ct, settings => settings.Analytics.SlowRequestThresholdMs = 1).ConfigureAwait(false);
            await using SmbTestClient client = await ConnectSmbAsync(node, ct).ConfigureAwait(false);
            // The threshold is one millisecond: a few megabytes written through the buffer pass it.
            string rows = String.Empty;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                await client.WriteAtAsync("slow" + attempt + ".bin", 0, new byte[4 * 1024 * 1024], ct).ConfigureAwait(false);
                await node.Server.Server.Analytics!.Flush.FlushNowAsync(ct).ConfigureAwait(false);
                rows = await node.Server.Client.GetStringAsync("/v1.0/admin/analytics/slow-requests?limit=100&protocol=Smb", ct).ConfigureAwait(false);
                if (rows.Contains("\"Smb\"", StringComparison.Ordinal)) break;
            }
            Check.True(rows.Contains("\"Smb\"", StringComparison.Ordinal), "a slow SMB request is listed: " + rows);
            Check.True(rows.Contains(node.Container, StringComparison.Ordinal), "with its container's name: " + rows);
        }
    }
}
